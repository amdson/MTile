using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Microsoft.Xna.Framework;
using MTile;
using Xunit;

namespace MTile.Tests.Presentation;

// Pass 10 (Plans/GAMEPLAY_VISUAL_POLISH.md §6A & §6C.2):
//   - SpriteBindings/rabbit/head.png keeps exact 250x336 registration with zero isolated margin specks
//     (and scarf/badger cutouts preserve dimensions + cooler far-limb tints).
//   - Assets/Tiles/moss_stone.png keeps calm interior seams so intact stone never reads as active damage.
//   - GrassField foreground tufts thin deterministically to ~60-70% with alternating low patches while
//     leaving the rear layer and TerrainBiome's shared density untouched.
//   - BlockPaintAction.Telegraph emits a hollow smoothed brush marker + open tile-aligned corner brackets
//     (no opaque filled boxes) in both block and spike modes, with clear charge-threshold feedback.
public class BlockBuildBrushAndTurfTests
{
    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "MTile.Core.csproj")))
            d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    // Minimal pure-C# 8-bit PNG decoder (no GraphicsDevice needed).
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
        int bpp = ct switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => throw new InvalidOperationException($"Unsupported PNG ct={ct}") };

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
            int inBase  = y * (stride + 1) + 1;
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

    private static List<(int Count, int MinX, int MinY, int MaxX, int MaxY)> AlphaComponents8(PngImage img, byte threshold = 1)
    {
        Assert.Equal(4, img.Bpp);
        int w = img.Width, h = img.Height;
        var vis = new bool[w * h];
        var comps = new List<(int, int, int, int, int)>();
        var q = new Queue<(int X, int Y)>();
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int idx = y * w + x;
            if (vis[idx] || img.Pixels[idx * 4 + 3] < threshold) continue;
            vis[idx] = true;
            q.Enqueue((x, y));
            int count = 0, minX = x, maxX = x, minY = y, maxY = y;
            while (q.Count > 0)
            {
                var (cx, cy) = q.Dequeue();
                count++;
                if (cx < minX) minX = cx;
                if (cx > maxX) maxX = cx;
                if (cy < minY) minY = cy;
                if (cy > maxY) maxY = cy;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = cx + dx, ny = cy + dy;
                    if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                    int nidx = ny * w + nx;
                    if (!vis[nidx] && img.Pixels[nidx * 4 + 3] >= threshold)
                    {
                        vis[nidx] = true;
                        q.Enqueue((nx, ny));
                    }
                }
            }
            comps.Add((count, minX, minY, maxX, maxY));
        }
        comps.Sort((a, b) => b.Item1.CompareTo(a.Item1));
        return comps;
    }

    // ── §6A.1 & §6A.2: Cutout hygiene and registration ──────────────────────────

    [Fact]
    public void RabbitHeadPng_Preserves250x336CanvasAndHasZeroIsolatedMarginSpecks()
    {
        string root = RepoRoot();
        var head = DecodePng(Path.Combine(root, "SpriteBindings", "rabbit", "head.png"));
        Assert.Equal(250, head.Width);
        Assert.Equal(336, head.Height);
        Assert.Equal((byte)6, head.ColorType);

        var comps = AlphaComponents8(head, threshold: 1);
        Assert.Single(comps);
        var (count, minX, minY, maxX, maxY) = comps[0];
        // Main head (ears, helmet, eye, whiskers, hatching) stays intact; margins stay clean.
        Assert.True(count > 22000, $"Expected full rabbit head artwork intact, got {count} px");
        Assert.InRange(minX, 0, 5);
        Assert.InRange(minY, 0, 5);
        Assert.InRange(maxX, 175, 190);
        Assert.InRange(maxY, 245, 260);

        // Verify binding registration stays aligned.
        var doc = SpriteBindingDocument.Load(Path.Combine(root, "SpriteBindings", "rabbit.json"));
        Assert.NotNull(doc);
        var headLayer = Assert.Single(doc!.Layers, l => l.Name == "head");
        Assert.Equal("rabbit/head.png", headLayer.Image);
        Assert.Equal(480, headLayer.OffsetX);
        Assert.Equal(34, headLayer.OffsetY);
    }

    [Fact]
    public void ScarfAndBadgerCutouts_PreserveExactCanvasDimensionsAndCoolerFarLimbs()
    {
        string root = RepoRoot();
        var scarf = DecodePng(Path.Combine(root, "SpriteBindings", "rabbit", "scarf.png"));
        Assert.Equal(152, scarf.Width);
        Assert.Equal(169, scarf.Height);
        Assert.Single(AlphaComponents8(scarf, threshold: 1));

        var badgerTorso = DecodePng(Path.Combine(root, "SpriteBindings", "badger", "torso.png"));
        Assert.Equal(274, badgerTorso.Width);
        Assert.Equal(279, badgerTorso.Height);
        Assert.Single(AlphaComponents8(badgerTorso, threshold: 1));

        foreach (string name in new[] { "rabbit.json", "badger.json" })
        {
            var doc = SpriteBindingDocument.Load(Path.Combine(root, "SpriteBindings", name));
            Assert.NotNull(doc);
            foreach (var layer in doc!.Layers)
            {
                if (!layer.Name.EndsWith("_far", StringComparison.Ordinal)) continue;
                Assert.False(string.IsNullOrEmpty(layer.Tint));
                string hex = layer.Tint!.TrimStart('#');
                int r = Convert.ToInt32(hex.Substring(0, 2), 16);
                int b = Convert.ToInt32(hex.Substring(4, 2), 16);
                Assert.True(b > r && r < 200,
                    $"{name} layer '{layer.Name}' far-limb tint '{layer.Tint}' should be darker and cooler than neutral grey.");
            }
        }
    }

    // ── §6A.4: Intact stone interior contrast ───────────────────────────────────

    [Fact]
    public void MossStoneTexture_Preserves512TileableCanvasWithCalmInteriorSeams()
    {
        string root = RepoRoot();
        var stone = DecodePng(Path.Combine(root, "Assets", "Tiles", "moss_stone.png"));
        Assert.Equal(512, stone.Width);
        Assert.Equal(512, stone.Height);
        Assert.Equal((byte)2, stone.ColorType);

        var lums = new float[stone.Width * stone.Height];
        for (int i = 0; i < lums.Length; i++)
            lums[i] = 0.299f * stone.Pixels[i * 3] + 0.587f * stone.Pixels[i * 3 + 1] + 0.114f * stone.Pixels[i * 3 + 2];
        Array.Sort(lums);
        float p01 = lums[lums.Length / 100];
        float p50 = lums[lums.Length / 2];

        // Softened interior joints keep p50 - p01 well below the old 44.4 harsh crack contrast,
        // while preserving visible stone structure (p50 - p01 >= 16).
        Assert.InRange(p50 - p01, 16f, 35f);

        // Seamless wrapping across horizontal edges.
        double seamDiff = 0;
        for (int y = 0; y < stone.Height; y++)
            seamDiff += Math.Abs(stone.Pixels[(y * stone.Width) * 3] - stone.Pixels[(y * stone.Width + stone.Width - 1) * 3]);
        Assert.True(seamDiff / stone.Height < 6.0, $"Expected seamless periodic wrap, mean edge delta = {seamDiff / stone.Height:F2}");
    }

    // ── §6A.3: GrassField foreground tuft thinning ──────────────────────────────

    [Fact]
    public void GrassField_FrontPassThinning_StaysWithin60To70PercentAndPreservesRearAndBiome()
    {
        // Shared TerrainBiome density must stay untouched.
        Assert.Equal(1f, TerrainBiome.Forest.TuftDensity);

        int legacyFront = 0, newFront = 0;
        int lowTufts = 0, normalTufts = 0;
        int rearTufts = 0;

        for (int gty = 38; gty <= 42; gty++)
        for (int gtx = -100; gtx < 100; gtx++)
        {
            // Rear layer stays 100% preserved.
            int rearCount = GrassField.CellTuftLayout(gtx, gty, front: false, out float rearScale);
            Assert.Equal(GrassField.TuftsPerCell, rearCount);
            Assert.Equal(1f, rearScale);
            rearTufts += rearCount;

            if (GrassField.LegacyFrontCellHasTuft(gtx, gty)) legacyFront++;

            int frontCount = GrassField.CellTuftLayout(gtx, gty, front: true, out float frontScale);
            // Strictly deterministic across repeated calls.
            int again = GrassField.CellTuftLayout(gtx, gty, front: true, out float againScale);
            Assert.Equal(frontCount, again);
            Assert.Equal(frontScale, againScale);

            Assert.InRange(frontCount, 0, 1);
            newFront += frontCount;
            if (frontCount == 1)
            {
                if (GrassField.IsLowFrontPatch(gtx, gty))
                {
                    Assert.Equal(GrassField.FrontLowPatchScale, frontScale);
                    Assert.True(frontScale < GrassField.FrontNormalScale);
                    lowTufts++;
                }
                else
                {
                    Assert.Equal(GrassField.FrontNormalScale, frontScale);
                    normalTufts++;
                }
            }
        }

        double keepRatio = (double)newFront / legacyFront;
        Assert.InRange(keepRatio, 0.60, 0.70);
        Assert.True(lowTufts > 0 && normalTufts > 0, "Both low and normal front patches should be represented.");
        Assert.True(newFront < rearTufts, "Foreground pass must stay sparser than the preserved rear layer.");

        // Flat-floor check (Island surface row gty=40): alternating low/normal patches without long uniform runs.
        int maxRun = 1, run = 1;
        bool prevLow = GrassField.IsLowFrontPatch(-50, 40);
        for (int gtx = -49; gtx < 50; gtx++)
        {
            bool curLow = GrassField.IsLowFrontPatch(gtx, 40);
            run = curLow == prevLow ? run + 1 : 1;
            if (run > maxRun) maxRun = run;
            prevLow = curLow;
        }
        Assert.True(maxRun <= GrassField.FrontPatchTiles * 2,
            $"Low/normal front turf patches should alternate every few tiles; longest uniform run was {maxRun} tiles.");
    }

    // ── §6C.2: Hollow build brush & open tile corners ───────────────────────────

    private static PhysicsBody DummyBody()
        => new(Polygon.CreateRegular(PlayerCharacter.Radius, 6), new Vector2(100f, 100f));

    [Fact]
    public void BlockPaintTelegraph_EmitsHollowRingAndOpenCellCorners_NoFilledBoxes()
    {
        var action = new BlockPaintAction();
        var body = DummyBody();
        var ballPos = new Vector2(36.7f, 48.2f);   // off-center inside cell (3, 4) for TileSize=11
        var vars = new ActionVars { BallPos = ballPos, SpikeMode = false, ChargeGesture = false };
        var t = new TelegraphList();

        action.Telegraph(t, body, in vars);

        Assert.True(t.Count >= 18, $"Expected 16 corner lines + 2 hollow rings, got {t.Count}");
        int ringsAtBall = 0, lines = 0;
        for (int i = 0; i < t.Count; i++)
        {
            var s = t[i];
            Assert.NotEqual(TelegraphKind.Box, s.Kind);
            Assert.NotEqual(TelegraphKind.RotatedRect, s.Kind);
            if (s.Kind == TelegraphKind.Ring)
            {
                // Smoothed brush marker stays centered on vars.BallPos (not snapped to cell center).
                Assert.Equal(ballPos, s.A);
                Assert.True(s.B.X > 1.5f && s.B.X < Chunk.TileSize * 0.5f);
                ringsAtBall++;
            }
            else if (s.Kind == TelegraphKind.Line)
            {
                lines++;
            }
        }
        Assert.Equal(2, ringsAtBall);   // warm-ink backing + foreground hollow ring
        Assert.Equal(16, lines);        // 4 corners x 2 arms x (backing + foreground)

        // Verify the open cell corners frame cell (3, 4) and leave every edge's midpoint open.
        var (gtx, gty) = BlockPaintAction.TargetCell(ballPos);
        Assert.Equal((3, 4), (gtx, gty));
        float cellLeft = gtx * Chunk.TileSize, cellTop = gty * Chunk.TileSize;
        float cellRight = cellLeft + Chunk.TileSize, cellBottom = cellTop + Chunk.TileSize;
        float midX = (cellLeft + cellRight) * 0.5f, midY = (cellTop + cellBottom) * 0.5f;

        bool sawTL = false, sawTR = false, sawBL = false, sawBR = false;
        for (int i = 0; i < t.Count; i++)
        {
            if (t[i].Kind != TelegraphKind.Line) continue;
            var a = t[i].A;
            var b = t[i].B;
            // Every corner arm must stay strictly short of the edge midpoint (open corners!).
            float len = Vector2.Distance(a, b);
            Assert.True(len < Chunk.TileSize * 0.5f, $"Corner bracket arm {len:F2} should leave cell edge open.");
            bool horizontal = MathF.Abs(a.Y - b.Y) < 0.01f;
            if (horizontal)
            {
                float lo = MathF.Min(a.X, b.X), hi = MathF.Max(a.X, b.X);
                Assert.False(lo <= midX && hi >= midX, "Horizontal corner arms must not cross cell midpoint.");
            }
            else
            {
                float lo = MathF.Min(a.Y, b.Y), hi = MathF.Max(a.Y, b.Y);
                Assert.False(lo <= midY && hi >= midY, "Vertical corner arms must not cross cell midpoint.");
            }
            if (a.X < midX && a.Y < midY) sawTL = true;
            if (a.X > midX && a.Y < midY) sawTR = true;
            if (a.X < midX && a.Y > midY) sawBL = true;
            if (a.X > midX && a.Y > midY) sawBR = true;
        }
        Assert.True(sawTL && sawTR && sawBL && sawBR, "All four cell corners must have open L-brackets.");
    }

    [Fact]
    public void BlockPaintTelegraph_SupportsSpikeModeNegativeCoordsAndChargeThresholdCue()
    {
        var action = new BlockPaintAction();
        var body = DummyBody();

        // Negative world coordinates still floor cleanly to discrete cell (-2, -1).
        var negPos = new Vector2(-13.4f, -4.2f);
        Assert.Equal((-2, -1), BlockPaintAction.TargetCell(negPos));

        // Block vs Spike mode: both hollow (no Box/RotatedRect), distinct foreground tint + cardinal thorn ticks in spike mode.
        var blockList = new TelegraphList();
        var blockVars = new ActionVars { BallPos = negPos, SpikeMode = false, ChargeGesture = false };
        action.Telegraph(blockList, body, in blockVars);

        var spikeList = new TelegraphList();
        var spikeVars = new ActionVars { BallPos = negPos, SpikeMode = true, ChargeGesture = false };
        action.Telegraph(spikeList, body, in spikeVars);

        Assert.True(spikeList.Count > blockList.Count, "Spike mode should add cardinal thorn ticks around the hollow ring.");
        Color blockRingColor = default, spikeRingColor = default;
        for (int i = 0; i < blockList.Count; i++)
        {
            Assert.NotEqual(TelegraphKind.Box, blockList[i].Kind);
            if (blockList[i].Kind == TelegraphKind.Ring) blockRingColor = blockList[i].Color;
        }
        for (int i = 0; i < spikeList.Count; i++)
        {
            Assert.NotEqual(TelegraphKind.Box, spikeList[i].Kind);
            Assert.NotEqual(TelegraphKind.RotatedRect, spikeList[i].Kind);
            if (spikeList[i].Kind == TelegraphKind.Ring) spikeRingColor = spikeList[i].Color;
        }
        Assert.NotEqual(blockRingColor, spikeRingColor);

        // Pre-threshold vs past-threshold charge cue: radius expands + cardinal armed ticks appear once threshold crossed.
        var preVars = new ActionVars
        {
            BallPos = new Vector2(50f, 50f),
            ChargeGesture = true,
            TimeInState = BlockPaintAction.EruptThresholdSeconds * 0.5f,
        };
        var armedVars = new ActionVars
        {
            BallPos = new Vector2(50f, 50f),
            ChargeGesture = true,
            TimeInState = BlockPaintAction.EruptThresholdSeconds + 0.1f,
            BallVel = new Vector2(260f, 0f),
        };
        Assert.False(BlockPaintAction.IsChargePastThreshold(in preVars));
        Assert.True(BlockPaintAction.IsChargePastThreshold(in armedVars));

        var preList = new TelegraphList();
        var armedList = new TelegraphList();
        action.Telegraph(preList, body, in preVars);
        action.Telegraph(armedList, body, in armedVars);

        float preRadius = 0f, armedRadius = 0f;
        for (int i = 0; i < preList.Count; i++)
        {
            Assert.NotEqual(TelegraphKind.Box, preList[i].Kind);
            if (preList[i].Kind == TelegraphKind.Ring) preRadius = preList[i].B.X;
        }
        for (int i = 0; i < armedList.Count; i++)
        {
            Assert.NotEqual(TelegraphKind.Box, armedList[i].Kind);
            if (armedList[i].Kind == TelegraphKind.Ring) armedRadius = armedList[i].B.X;
        }
        Assert.True(armedRadius > preRadius, $"Armed charge ring ({armedRadius}) should expand past pre-threshold ({preRadius}).");
        Assert.True(armedList.Count > preList.Count, "Crossing release threshold should add armed cardinal ticks.");
    }
}
