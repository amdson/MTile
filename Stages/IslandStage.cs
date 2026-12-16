using System;
using Microsoft.Xna.Framework;

namespace MTile;

// island: a small floating island over the void — the ring-out duel arena. A flat
// turfed top (dirt, which the forest skin grasses) over a stone keel that tapers to the
// rim, flanked by four small floating satellite islands (two symmetric pairs: upper
// aerial perches and lower recovery islets, 12-25 blocks out from the main rims) hanging
// in open air with clear void beside and beneath them. Stage.VoidY puts a kill plane
// well below the keels: fall that far and you are KO'd and respawn at your start.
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

    // Deterministic spec for a small floating satellite island flanking the main deck.
    // Spans x in [MidX - HalfWidth .. MidX + HalfWidth - 1], width = 2 * HalfWidth.
    private readonly struct SatelliteIsland
    {
        public readonly int   MidX;
        public readonly int   Surface;
        public readonly int   HalfWidth;      // radius in blocks (5..9)
        public readonly int   RimDepth;
        public readonly int   KeelDepth;
        public readonly int   MinKeelStone;
        public readonly float DirtMean;
        public readonly float WavePhase;
        public readonly int   RaggedSeed;

        public SatelliteIsland(int midX, int surface, int halfWidth, int rimDepth, int keelDepth,
                               int minKeelStone, float dirtMean, float wavePhase, int raggedSeed)
        {
            MidX = midX; Surface = surface; HalfWidth = halfWidth;
            RimDepth = rimDepth; KeelDepth = keelDepth; MinKeelStone = minKeelStone;
            DirtMean = dirtMean; WavePhase = wavePhase; RaggedSeed = raggedSeed;
        }
    }

    // Four symmetric satellite islands mirrored across the main island's midpoint (79.5):
    //   - Upper aerial perches (radius 6, 12 tiles wide, y=28): x in [28..39] and [120..131]
    //     12-tile air gap from main rims (52 / 107), center 18 tiles out horizontally.
    //   - Lower recovery islets (radius 8, 16 tiles wide, y=46): x in [20..35] and [124..139]
    //     16-tile air gap from main rims (52 / 107), center 24 tiles out horizontally,
    //     11+ tiles of clear sky beneath the upper perches and 33+ tiles of void below.
    private static readonly SatelliteIsland[] IslandSatellites =
    {
        new(midX:  34, surface: 28, halfWidth: 6, rimDepth: 2, keelDepth: 4, minKeelStone: 1, dirtMean: 1.9f, wavePhase: 0.70f, raggedSeed: 1),
        new(midX: 126, surface: 28, halfWidth: 6, rimDepth: 2, keelDepth: 4, minKeelStone: 1, dirtMean: 1.9f, wavePhase: 2.10f, raggedSeed: 2),
        new(midX:  28, surface: 46, halfWidth: 8, rimDepth: 2, keelDepth: 6, minKeelStone: 2, dirtMean: 2.4f, wavePhase: 1.40f, raggedSeed: 0),
        new(midX: 132, surface: 46, halfWidth: 8, rimDepth: 2, keelDepth: 6, minKeelStone: 2, dirtMean: 2.4f, wavePhase: 2.90f, raggedSeed: 1),
    };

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

    private static int SatelliteDepth(in SatelliteIsland s, int x)
    {
        float u = x - s.MidX + 0.5f;
        float t = u / s.HalfWidth;
        if (MathF.Abs(t) >= 1f) return 0;
        int ragged = ((x * 7 + x / 3 + s.RaggedSeed) % 3 + 3) % 3 == 0 ? 1 : 0;
        return s.RimDepth + (int)(s.KeelDepth * MathF.Sqrt(1f - t * t)) + ragged;
    }

    private static int SatelliteDirtDepth(in SatelliteIsland s, int x, int totalDepth)
    {
        float u = x - s.MidX + 0.5f;
        float t = u / s.HalfWidth;
        float wave = 0.70f * MathF.Sin(0.45f * u + s.WavePhase)
                   + 0.35f * MathF.Sin(0.85f * u + s.WavePhase * 1.7f);
        float taper = 1f - 0.35f * t * t;
        int raw = (int)MathF.Floor((s.DirtMean + wave) * taper + 0.5f);
        int maxDirt = Math.Max(IslandMinDirt, totalDepth - s.MinKeelStone);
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

        for (int i = 0; i < IslandSatellites.Length; i++)
        {
            ref readonly var s = ref IslandSatellites[i];
            int sDepth = SatelliteDepth(in s, x);
            if (sDepth <= 0) continue;
            int sd = y - s.Surface;
            if (sd >= 0 && sd < sDepth)
                return sd < SatelliteDirtDepth(in s, x, sDepth) ? DuelDirt : DuelStone;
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
            Backdrop    = CreateFloatingIslandBackdrop(IslandSurface),
            Populate    = _ => { },
        });
    }
}
