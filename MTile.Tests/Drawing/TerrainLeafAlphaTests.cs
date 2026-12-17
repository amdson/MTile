using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using Microsoft.Xna.Framework;
using MTile;
using Xunit;

namespace MTile.Tests;

// The +1 canopy is drawn over the players, so Assets/Tiles/leaves.png is see-through by
// design (TODO group D, D4). These pin the two halves of that without a graphics device:
// the checked-in PNG really carries partial alpha, and BiomeSkin's alpha handling keeps
// opaque materials untouched while ignoring transparent texels in the flat stand-in.
public class TerrainLeafAlphaTests
{
    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null)
        {
            if (File.Exists(Path.Combine(d.FullName, "MTile.Core.csproj"))) return d.FullName;
            d = d.Parent;
        }
        throw new DirectoryNotFoundException("repo root");
    }

    [Fact]
    public void LeavesPng_IsRgbaWithAiryOpeningsAndTranslucentClumps()
    {
        var px = DecodeRgba8(Path.Combine(RepoRoot(), "Assets", "Tiles", "leaves.png"), out int w, out int h);
        Assert.Equal(512, w);
        Assert.Equal(512, h);

        int open = 0, partial = 0, opaque = 0;
        foreach (var c in px)
        {
            if (c.A < 77) open++;            // < 0.30
            if (c.A > 0 && c.A < 255) partial++;
            if (c.A == 255) opaque++;
        }
        float n = px.Length;
        Assert.True(partial / n > 0.9f, $"partial alpha share {partial / n:P1}");
        Assert.True(open / n is > 0.15f and < 0.45f, $"opening share {open / n:P1}");
        Assert.True(opaque / n < 0.05f, $"opaque share {opaque / n:P1}");

        // The flat stand-in (HUD swatch, particles, seams) stays a leaf green.
        var avg = BiomeSkin.AlphaWeightedAverage(px);
        Assert.True(avg.G > avg.R && avg.G > avg.B, $"average {avg}");
    }

    [Fact]
    public void AlphaWeightedAverage_IgnoresTransparentTexels_AndIsSafeWhenAllClear()
    {
        var data = new[]
        {
            new Color(0, 200, 0, 255),
            new Color(0, 100, 0, 255),
            new Color(255, 0, 255, 0),    // KNI keeps junk RGB under alpha 0
            new Color(0, 0, 0, 0),        // DesktopGL zeroes it
        };
        Assert.Equal(new Color(0, 150, 0, 255), BiomeSkin.AlphaWeightedAverage(data));

        var clear = new[] { new Color(10, 20, 30, 0), new Color(0, 0, 0, 0) };
        Assert.Equal(new Color(0, 0, 0, 255), BiomeSkin.AlphaWeightedAverage(clear));

        // Opaque input: the same integer mean the unweighted average gave.
        var opaque = new[] { new Color(1, 2, 3, 255), new Color(4, 6, 9, 255), new Color(7, 7, 7, 255) };
        Assert.Equal(new Color(4, 5, 6, 255), BiomeSkin.AlphaWeightedAverage(opaque));
    }

    [Fact]
    public void Premultiply_LeavesOpaqueTexelsBitIdentical_AndScalesTranslucentOnes()
    {
        var opaque = new Color(123, 45, 67, 255);
        Assert.Equal(opaque.PackedValue, BiomeSkin.Premultiply(opaque).PackedValue);

        var half = BiomeSkin.Premultiply(new Color(200, 100, 50, 128));
        Assert.Equal(128, half.A);
        Assert.InRange(half.R, 99, 101);
        Assert.InRange(half.G, 49, 51);
        Assert.InRange(half.B, 24, 26);

        Assert.Equal(0u, BiomeSkin.Premultiply(new Color(255, 0, 255, 0)).PackedValue);
    }

    // Minimal PNG reader for the generator's output: 8-bit RGBA, non-interlaced.
    private static Color[] DecodeRgba8(string path, out int w, out int h)
    {
        var bytes = File.ReadAllBytes(path);
        int pos = 8;
        w = h = 0;
        var idat = new MemoryStream();
        while (pos < bytes.Length)
        {
            int len = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos));
            string type = System.Text.Encoding.ASCII.GetString(bytes, pos + 4, 4);
            var body = bytes.AsSpan(pos + 8, len);
            if (type == "IHDR")
            {
                w = BinaryPrimitives.ReadInt32BigEndian(body);
                h = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                Assert.Equal(8, body[8]);    // bit depth
                Assert.Equal(6, body[9]);    // colour type: RGBA
                Assert.Equal(0, body[12]);   // not interlaced
            }
            else if (type == "IDAT") idat.Write(body);
            else if (type == "IEND") break;
            pos += 12 + len;
        }
        idat.Position = 0;
        var raw = new MemoryStream();
        using (var z = new ZLibStream(idat, CompressionMode.Decompress)) z.CopyTo(raw);
        var data = raw.ToArray();

        const int Bpp = 4;
        int stride = w * Bpp;
        var cur = new byte[stride];
        var prev = new byte[stride];
        var px = new Color[w * h];
        for (int y = 0; y < h; y++)
        {
            int row = y * (stride + 1);
            byte filter = data[row];
            for (int i = 0; i < stride; i++)
            {
                int x = data[row + 1 + i];
                int a = i >= Bpp ? cur[i - Bpp] : 0, b = prev[i], c = i >= Bpp ? prev[i - Bpp] : 0;
                cur[i] = (byte)(filter switch
                {
                    0 => x,
                    1 => x + a,
                    2 => x + b,
                    3 => x + ((a + b) >> 1),
                    4 => x + Paeth(a, b, c),
                    _ => throw new InvalidDataException($"filter {filter}"),
                });
            }
            for (int xx = 0; xx < w; xx++)
                px[y * w + xx] = new Color(cur[xx * 4], cur[xx * 4 + 1], cur[xx * 4 + 2], cur[xx * 4 + 3]);
            (cur, prev) = (prev, cur);
        }
        return px;
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
