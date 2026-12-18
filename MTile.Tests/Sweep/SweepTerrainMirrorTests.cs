using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Left/right mirror symmetry of the build cascade (TERRAIN_FINDINGS.md). A universal
// invariant: mirrored terrain + mirrored input gives the mirrored result. A lump of build
// mass dropped on the centre column of a left/right symmetric floor is its own mirror
// image, so what it builds must be symmetric about that column.
public class SweepTerrainMirrorTests
{
    private readonly ITestOutputHelper _out;
    public SweepTerrainMirrorTests(ITestOutputHelper o) { _out = o; }

    // Symmetric about column C: floor at row 10, optional symmetric pit.
    private const int C = 12, Wd = 25, Ht = 14;
    private static ChunkMap Arena(int pitHalf, int pitDepth)
    {
        var sb = new StringBuilder();
        for (int y = 0; y < Ht; y++)
        {
            for (int x = 0; x < Wd; x++)
            {
                bool solid = y >= 10 && !(pitHalf > 0 && Math.Abs(x - C) < pitHalf && y < 10 + pitDepth);
                sb.Append(solid ? 'X' : '.');
            }
            sb.Append('\n');
        }
        var m = AsciiTerrain.FromAscii(sb.ToString(), 0, 0);
        m.RecomputeTerrainHash();
        return m;
    }

    private static List<string> Asym(ChunkMap m)
    {
        var bad = new List<string>();
        for (int y = 0; y < Ht; y++)
            for (int d = 1; d <= C; d++)
            {
                char l = SweepTerrainHarness.Glyph(m, C - d, y), r = SweepTerrainHarness.Glyph(m, C + d, y);
                if (l != r) bad.Add($"({C - d},{y})='{l}' vs ({C + d},{y})='{r}'");
            }
        return bad;
    }

    public static IEnumerable<object[]> Lumps()
    {
        foreach (int pit in new[] { 0, 2, 3 })
            foreach (float mass in new[] { 3f, 6f, 10f, 16f, 25f, 40f })
                yield return new object[] { pit, mass };
    }

    [Theory]
    [MemberData(nameof(Lumps))]
    public void SweepTerrainMirror_LumpOnTheCentreColumn_BuildsASymmetricMound(int pitHalf, float mass)
    {
        var m = Arena(pitHalf, 3);
        int y0 = pitHalf > 0 ? 12 : 9;   // the open cell on the floor (pit bottom when there is a pit)
        int committed = m.Mass.Deposit(m, C, y0, mass, TileType.Dirt, owner: BlockOwnership.Player1);
        var immediate = Asym(m);
        for (int i = 0; i < 240; i++) m.TickSprouts(1f / 60f);
        var after = Asym(m);
        float left = m.Mass.Entries.Values.Sum(b => b.Amount);
        _out.WriteLine($"pit half-width {pitHalf}, lump {mass}: committed {committed}, pooled mass left {left:F3}, asymmetric cells right after the deposit {immediate.Count}, after growth {after.Count}");
        _out.WriteLine(SweepTerrainHarness.Ascii(m, 0, 0, Wd, Ht));
        Assert.True(immediate.Count == 0 && after.Count == 0,
            $"a lump of {mass} on the centre column of a symmetric arena built an asymmetric mound: {string.Join(", ", (immediate.Count > 0 ? immediate : after).Take(8))}\n" +
            SweepTerrainHarness.Ascii(m, 0, 0, Wd, Ht));
    }

    // Mass conservation in the cascade. The only documented sinks are commits, spill
    // past MaxSpillDepth / into unsupported air, and the slow bleed (TileMassField.cs
    // header). Here the deposit cell is a one-cell pocket in a thick solid block: the
    // first unit commits, the rest pools in the walls in shares far below the depth limit
    // and with no air to die in, so committed + pooled must equal what was deposited.
    // DepositAt ends with `_mass.Remove(key)` / `_mass[key] = cur` (TileMassField.cs:146-147)
    // AFTER its Spill recursion, which overwrites whatever that recursion pooled back into
    // the cell it started from.
    [Theory]
    [InlineData(5f)]
    [InlineData(9f)]
    [InlineData(13f)]
    public void SweepTerrainMirror_LumpInASealedPocket_ConservesMass(float mass)
    {
        var sb = new StringBuilder();
        for (int y = 0; y < 21; y++) { for (int x = 0; x < 21; x++) sb.Append(x == 10 && y == 10 ? '.' : 'X'); sb.Append('\n'); }
        var m = AsciiTerrain.FromAscii(sb.ToString(), 0, 0);
        m.RecomputeTerrainHash();
        int committed = m.Mass.Deposit(m, 10, 10, mass, TileType.Dirt, owner: BlockOwnership.Player1);
        float pooled = m.Mass.Entries.Values.Sum(b => b.Amount);
        var cells = string.Join(" ", m.Mass.Entries.OrderBy(k => k.Key.gty).ThenBy(k => k.Key.gtx).Select(k => $"{k.Key}:{k.Value.Amount:0.###}"));
        _out.WriteLine($"deposited {mass}: committed {committed}, pooled {pooled:0.###} -> unaccounted {mass - committed - pooled:0.###}\n  buckets {cells}");
        Assert.True(MathF.Abs(committed + pooled - mass) < 1e-3f,
            $"deposited {mass} into a sealed one-cell pocket: {committed} committed + {pooled:0.###} pooled = {committed + pooled:0.###}; {mass - committed - pooled:0.###} vanished. Buckets: {cells}");
    }
}
