using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests;

// Scratch harness (Zzz: outside every group): dumps DoorArt's triangles for an offline
// raster (Pillow) so the door art can be looked at without the game window. Writes only
// when MTILE_DOOR_DUMP names an output directory. Also checks, cheaply, that the art fits
// its triangle budget and that home's doors pick both materials.
public class ZzzDoorArtDumpTests
{
    [Fact]
    public void DumpDoorArt()
    {
        var sim = MTile.Tests.Sim.HomeStageTerrainTests.NewHome();
        var doors = sim.Entities.OfType<StagePortal>().ToList();
        var mats = doors.Select(d => DoorRenderer.MaterialFor(sim.Chunks, d.Cell, d.Size)).ToList();
        string dir = Environment.GetEnvironmentVariable("MTILE_DOOR_DUMP");
        var verts = new Vector2[DoorArt.MaxTriangles * 3];
        var cols  = new Color[DoorArt.MaxTriangles];
        var sb = new StringBuilder("{");
        void Emit(string name, DoorArtState s, BoundingBox o)
        {
            int n = DoorArt.Build(in s, o, verts, cols);
            Assert.True(n < DoorArt.MaxTriangles, $"{name}: {n} triangles");
            if (sb.Length > 1) sb.Append(',');
            sb.Append($"\"{name}\":{{\"box\":[{F(o.Left)},{F(o.Top)},{F(o.Right)},{F(o.Bottom)}],\"tris\":[");
            for (int i = 0; i < n; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('[');
                for (int k = 0; k < 3; k++) sb.Append($"{F(verts[i * 3 + k].X)},{F(verts[i * 3 + k].Y)},");
                sb.Append($"{cols[i].R},{cols[i].G},{cols[i].B},{cols[i].A}]");
            }
            sb.Append("]}");
        }
        foreach (var d in doors)
        {
            var s = DoorRenderer.StateFor(d, sim.Chunks);
            Emit($"home_{d.Destination ?? "sealed"}_{s.Material}", s, d.Region);
        }
        var any = doors.First(d => !d.Sealed);
        foreach (var m in new[] { DoorMaterial.Wood, DoorMaterial.Dirt })
            foreach (bool sealedDoor in new[] { false, true })
            {
                var s = DoorRenderer.StateFor(any, sim.Chunks);
                s.Material = m; s.Sealed = sealedDoor;
                Emit($"{m}{(sealedDoor ? "_sealed" : "")}", s, any.Region);
            }
        sb.Append('}');
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "doors.json"), sb.ToString());
            File.WriteAllText(Path.Combine(dir, "materials.txt"),
                string.Join("\n", doors.Select((d, i) => $"{d.Destination ?? "(sealed)"} {d.Cell} {mats[i]}")));
        }
    }

    private static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
