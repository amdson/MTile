using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;

namespace MTile.Tests.Sweep;

// Real-Simulation rig for the terrain sweep: one or two players on a left/right symmetric
// STONE floor (breakable and buildable, unlike SweepCombatRig's hardened floor), with an
// optional pit cut into it at the centre line.
internal sealed class SweepTerrainRig
{
    public const float Ts = Chunk.TileSize;
    public const int Width = 64, FloorRow = 20;
    public static readonly float MidX = Width * 0.5f * Ts;

    public Simulation Sim;
    public PlayerCharacter P0, P1;
    public ChunkMap Chunks => Sim.Chunks;

    // pitWidth/pitDepth carve a pit centred on the centre line (0 = flat floor).
    public static ChunkMap Floor(int pitWidth = 0, int pitDepth = 0)
    {
        var rows = new List<string>();
        int pitL = Width / 2 - pitWidth / 2, pitR = pitL + pitWidth - 1;
        for (int y = 0; y < 32; y++)
        {
            var sb = new StringBuilder();
            for (int x = 0; x < Width; x++)
            {
                bool solid = y >= FloorRow;
                if (solid && pitWidth > 0 && x >= pitL && x <= pitR && y < FloorRow + pitDepth) solid = false;
                sb.Append(solid ? 'X' : '.');
            }
            rows.Add(sb.ToString());
        }
        var chunks = SimTerrain.FromAscii(string.Join("\n", rows), 0, 0);
        // Hardened walls at both ends + a hardened bottom so nothing falls out.
        for (int y = 0; y < 32; y++) { chunks.EditorSetCell(0, y, TileState.Solid, TileType.Hardened); chunks.EditorSetCell(Width - 1, y, TileState.Solid, TileType.Hardened); }
        for (int x = 0; x < Width; x++) chunks.EditorSetCell(x, 31, TileState.Solid, TileType.Hardened);
        chunks.RecomputeTerrainHash();
        return chunks;
    }

    public static SweepTerrainRig One(Vector2 at, ChunkMap floor = null, int settle = 40)
    {
        var sim = new Simulation(floor ?? Floor(), at);
        var rig = new SweepTerrainRig { Sim = sim, P0 = sim.Player };
        for (int i = 0; i < settle; i++) sim.Step(Idle(rig.P0.Body.Position));
        return rig;
    }

    public static SweepTerrainRig Two(float gap, ChunkMap floor = null, int settle = 40)
    {
        float y = FloorRow * Ts - 14f;
        var sim = new Simulation(floor ?? Floor(), new Vector2(MidX - gap * 0.5f, y));
        var (p1, _) = sim.AddSecondaryPlayer(new Vector2(MidX + gap * 0.5f, y));
        var rig = new SweepTerrainRig { Sim = sim, P0 = sim.Player, P1 = p1 };
        for (int i = 0; i < settle; i++) rig.Step(Idle(rig.P0.Body.Position), Idle(rig.P1.Body.Position));
        return rig;
    }

    public static PlayerInput Idle(Vector2 aim) => new() { MouseWorldPosition = aim };
    public void Step(PlayerInput i0, PlayerInput i1) => Sim.Step(i0, i1);

    public static Vector2 Cell(int gtx, int gty) => new((gtx + 0.5f) * Ts, (gty + 0.5f) * Ts);
    public static (int x, int y) CellOf(Vector2 p) => ((int)MathF.Floor(p.X / Ts), (int)MathF.Floor(p.Y / Ts));

    public static PlayerInput Mirror(PlayerInput i)
    {
        var m = i;
        m.Left = i.Right; m.Right = i.Left;
        m.MouseWorldPosition = new Vector2(2f * MidX - i.MouseWorldPosition.X, i.MouseWorldPosition.Y);
        return m;
    }

    // ASCII around a world point with the players drawn as P / Q (centre cell).
    public string Dump(Vector2 around, int rx = 8, int ry = 6)
    {
        var (cx, cy) = CellOf(around);
        var p0 = CellOf(P0.Body.Position);
        var p1 = P1 != null ? CellOf(P1.Body.Position) : (int.MinValue, int.MinValue);
        var sb = new StringBuilder();
        for (int y = cy - ry; y <= cy + ry; y++)
        {
            sb.Append($"{y,4} ");
            for (int x = cx - rx; x <= cx + rx; x++)
            {
                char ch = SweepTerrainHarness.Glyph(Chunks, x, y);
                if ((x, y) == p0) ch = ch == '.' ? 'P' : 'p';     // lower case = centre inside a non-empty cell
                else if ((x, y) == p1) ch = ch == '.' ? 'Q' : 'q';
                sb.Append(ch);
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static bool CentreInSolid(ChunkMap m, PlayerCharacter p)
    {
        var (x, y) = CellOf(p.Body.Position);
        return m.GetCellState(x, y) == TileState.Solid;
    }
}
