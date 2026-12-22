using System;
using Microsoft.Xna.Framework;

namespace MTile;

// island: a small floating island over the void — the ring-out duel arena. A flat
// turfed top (dirt, which the forest skin grasses) over a stone keel that tapers to the
// rim, alone in open air: nothing beside it to run to. Stage.VoidY puts a kill plane well
// below the keel (fall that far and you are KO'd and respawn at your start), and
// Stage.WindY a gale over the top (World/HighWind.cs).
// Built in code like the duel rooms, so both peers construct the identical map. Every
// chunk of the box exists (empty), so blocks can be built out over the drop; outside
// the box there is only air.
public static partial class Stages
{
    // All in tiles. The box is 160 x 96; the main island's top surface is row IslandSurface.
    private const int IslandW = 160, IslandH = 96, IslandMidX = 80, IslandSurface = 40;
    private const int IslandHalfWidth = 28;      // 56 tiles rim to rim: x in [52..107]
    private const float IslandDirtMean = 3.2f;   // average turf + soil rows over the stone
    private const int IslandMinDirt = 1;         // keep the top turf row intact rim to rim
    private const int IslandMinKeelStone = 2;    // keep stone beneath dirt even at the rim
    private const int IslandRimDepth = 2, IslandKeelDepth = 12;   // thickness at the rim, extra at the centre
    private const int IslandVoidRow = 88;        // kill plane: 48 tiles under the surface

    // Main island thickness (tiles) in column x; 0 outside the island. A half-ellipse keel
    // with a little deterministic raggedness underneath.
    private static int IslandDepth(int x)
    {
        float t = (x - IslandMidX + 0.5f) / IslandHalfWidth;
        if (MathF.Abs(t) >= 1f) return 0;
        int ragged = (x * 7 + x / 3) % 3 == 0 ? 1 : 0;
        return IslandRimDepth + (int)(IslandKeelDepth * MathF.Sqrt(1f - t * t)) + ragged;
    }

    // Deterministic wavy dirt-to-stone boundary depth (tiles below IslandSurface) in
    // column x. Layered incommensurate sine waves with a gentle rim taper give an organic
    // soil contour whose adjacent-column step stays <= 1 tile, while clamping preserves
    // both the grassed turf cap on top and a stone keel underneath.
    private static int IslandDirtDepth(int x, int totalDepth)
    {
        float u = x - IslandMidX + 0.5f;
        float t = u / IslandHalfWidth;
        float wave = 1.25f * MathF.Sin(0.26f * u + 0.35f)
                   + 0.65f * MathF.Sin(0.53f * u + 1.80f)
                   + 0.25f * MathF.Sin(0.89f * u + 0.90f);
        float taper = 1f - 0.30f * t * t;
        int raw = (int)MathF.Floor((IslandDirtMean + wave) * taper + 0.5f);
        int maxDirt = Math.Max(IslandMinDirt, totalDepth - IslandMinKeelStone);
        return Math.Clamp(raw, IslandMinDirt, maxDirt);
    }

    private static char IslandCell(int x, int y)
    {
        int totalDepth = IslandDepth(x);
        if (totalDepth > 0)
        {
            int d = y - IslandSurface;
            if (d >= 0 && d < totalDepth)
                return d < IslandDirtDepth(x, totalDepth) ? DuelDirt : DuelStone;
        }

        return DuelAir;
    }

    internal static StageBackdrop CreateFloatingIslandBackdrop(int surfaceRow) => new()
    {
        SurfaceY         = surfaceRow * Chunk.TileSize,
        LiftFrac         = 0.267f,
        ParallaxYScale   = 0.68f,
        RayStrength      = 0.64f,
        WashColor        = new Color(145, 174, 181),
        WashAlpha        = 0.36f,
        FloatingVoidMist = true,
    };

    private static void RegisterIsland()
    {
        Register(new Stage {
            Name        = "island",
            Versus      = true,
            Terrain     = () => DuelChunks(IslandW, IslandH, IslandCell),
            PlayerSpawn = DuelSpawn(IslandMidX - 14, IslandSurface),
            SecondSpawn = DuelSpawn(IslandMidX + 13, IslandSurface),
            VoidY       = IslandVoidRow * Chunk.TileSize,
            WindY       = HighWind.LineAbove(IslandSurface),
            Backdrop    = CreateFloatingIslandBackdrop(IslandSurface),
            Populate    = _ => { },
        });
    }
}
