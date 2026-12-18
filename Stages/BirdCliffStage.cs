using System;
using Microsoft.Xna.Framework;

namespace MTile;

// bird_cliff: survival minigame set on a high, narrow stone pillar capped by a thick
// layer of dirt. Both living-root regeneration and rot overlays infest the cliff:
// digging/peeling dirt clods rapidly weaves the ground back (no tunneling bunkers),
// while building defensive walls or bridges onto the cliff rapidly rots away.
// Flocks of DiveBirds escalate over time, alternating between skyward swarming passes
// and dodgeable / swattable high-knockback swoops. Fall into the void and the run resets.
//
// StageVars layout (all snapshotted with Simulation for exact rollback):
//   [0] run survival frames (resets on player KO)
//   [1] last seen PlayerDeaths (detects KO on next tick)
//   [2] best survival frames across runs
//   [3] birds defeated this run
//   [4] next frame eligible to spawn another bird
//   [5] total birds spawned this run (deterministic side/altitude seed)
//   [6] previous frame's live DiveBird count (delta tracks kills)
//   [7] current live DiveBird count (read by BirdCliffHud)
public static partial class Stages
{
    public const int BirdCliffW         = 144;
    public const int BirdCliffH         = 112;
    public const int BirdCliffMidX      = 72;
    public const int BirdCliffSurface   = 42;
    public const int BirdCliffHalfTop   = 9;     // 18 tiles wide at the crown: x in [63..80]
    public const int BirdCliffMinDirt   = 5;     // thick dirt cap for peeling clods
    public const int BirdCliffMaxDirt   = 7;
    public const int BirdCliffVoidRow   = 100;   // 58 tiles below the crown
    public const int BirdCliffBottomRow = 107;   // stone spire continues into the void mist

    private const int BirdCliffInitialFlock = 2;
    private const int BirdCliffMaxFlock     = 12;
    private const int BirdCliffRampSeconds  = 10;    // +1 target flock size every 10s
    private const int BirdCliffBaseSpawnCd  = 150;   // 2.5s between reinforcements early
    private const int BirdCliffMinSpawnCd   = 84;    // 1.4s between reinforcements late

    // Half-width of the narrow spire at row y (tiles). Narrows monotonically with depth
    // (slightly offset asymmetric rock steps) so every step below the crown is an inward
    // overhang — leaving zero standable ledges anywhere along the column.
    private static readonly int[] BirdCliffLeftStepDepths  = { 6, 13, 21, 30, 41, 53 };
    private static readonly int[] BirdCliffRightStepDepths = { 7, 15, 24, 34, 45, 57 };

    private static void BirdCliffRowSpan(int y, out int leftX, out int rightX)
    {
        int d = y - BirdCliffSurface;
        if (d < 0 || y > BirdCliffBottomRow)
        {
            leftX = 1; rightX = 0;
            return;
        }

        int leftIndent = 0;
        for (int i = 0; i < BirdCliffLeftStepDepths.Length; i++)
        {
            if (d >= BirdCliffLeftStepDepths[i]) leftIndent++;
            else break;
        }

        int rightIndent = 0;
        for (int i = 0; i < BirdCliffRightStepDepths.Length; i++)
        {
            if (d >= BirdCliffRightStepDepths[i]) rightIndent++;
            else break;
        }

        leftX  = BirdCliffMidX - BirdCliffHalfTop + leftIndent;
        rightX = BirdCliffMidX + BirdCliffHalfTop - 1 - rightIndent;
    }

    // Thick dirt cap thickness (5..7 tiles) at column x, with mild 1-tile wave along the
    // dirt/stone boundary.
    private static int BirdCliffDirtDepth(int x)
    {
        float u = x - BirdCliffMidX + 0.5f;
        float wave = 0.75f * MathF.Sin(0.42f * u + 0.4f)
                   + 0.35f * MathF.Cos(0.78f * u + 1.1f);
        int raw = (int)MathF.Floor(6.0f + wave + 0.5f);
        return Math.Clamp(raw, BirdCliffMinDirt, BirdCliffMaxDirt);
    }

    private static char BirdCliffCell(int x, int y)
    {
        BirdCliffRowSpan(y, out int lx, out int rx);
        if (x < lx || x > rx) return DuelAir;
        int d = y - BirdCliffSurface;
        return d < BirdCliffDirtDepth(x) ? DuelDirt : DuelStone;
    }

    private static ChunkMap BuildBirdCliffTerrain()
    {
        var chunks = DuelChunks(BirdCliffW, BirdCliffH, BirdCliffCell);

        // Apply both Living Root regeneration and Rot overlays simultaneously across
        // every cell of the cliff (dirt cap + stone pillar):
        //   - Living Root rapidly regenerates dug/peeled blocks so you can harvest dirt
        //     clods without tunneling into a bunker inside the pillar.
        //   - Rot rapidly decays any blocks built on top of or out from the cliff.
        for (int y = BirdCliffSurface; y <= BirdCliffBottomRow; y++)
        {
            BirdCliffRowSpan(y, out int lx, out int rx);
            for (int x = lx; x <= rx; x++)
            {
                if (chunks.GetCellState(x, y) != TileState.Solid) continue;
                var type = chunks.GetCellType(x, y);
                chunks.LivingRoots.Add(x, y, type);
                chunks.RotOverlay.Add(x, y);
            }
        }

        return chunks;
    }

    private static Vector2 BirdCliffSpawnPoint(int spawnSeq)
    {
        float centerX  = BirdCliffMidX * Chunk.TileSize;
        float surfaceY = BirdCliffSurface * Chunk.TileSize;
        int side       = (spawnSeq & 1) == 0 ? -1 : 1;
        // Pure deterministic spread across high left/right skies.
        uint h = (uint)(spawnSeq * 747796405 + 2891336453);
        h ^= h >> 15;
        float distX = 165f + (h % 85u);
        float riseY = 75f + ((h >> 8) % 45u);
        return new Vector2(centerX + side * distX, surfaceY - riseY);
    }

    private static void SpawnBirdCliffBird(Simulation g, int spawnSeq)
    {
        var pos  = BirdCliffSpawnPoint(spawnSeq);
        var bird = new DiveBirdEnemy(pos);
        bird.ConfigureCliffVariant();
        g.SpawnEntity(bird);
    }

    private static void SpawnInitialBirdCliffFlock(Simulation g)
    {
        var v = g.StageVars;
        for (int i = 0; i < BirdCliffInitialFlock; i++)
        {
            SpawnBirdCliffBird(g, v[5]);
            v[5]++;
        }
        v[4] = g.Frame + BirdCliffBaseSpawnCd;
        v[6] = BirdCliffInitialFlock;
        v[7] = BirdCliffInitialFlock;
    }

    private static void ResetBirdCliffRun(Simulation g)
    {
        var sv = g.StageVars;
        sv[1] = g.PlayerDeaths;
        if (sv[0] > sv[2]) sv[2] = sv[0];
        sv[0] = 0;
        sv[3] = 0;
        sv[5] = 0;

        // Clear all surviving birds from the previous attempt immediately.
        for (int i = 0; i < g.Entities.Count; i++)
        {
            var e = g.Entities[i];
            if (e.Kind == EntityKind.DiveBird && !e.IsDead)
                e.Health = 0f;
        }

        SpawnInitialBirdCliffFlock(g);
    }

    private static void PopulateBirdCliff(Simulation g)
    {
        var v = g.StageVars;
        v[0] = 0;
        v[1] = g.PlayerDeaths;
        v[2] = 0;
        v[3] = 0;
        v[4] = 0;
        v[5] = 0;
        v[6] = 0;
        v[7] = 0;

        SpawnInitialBirdCliffFlock(g);

        // Immediately clear & reset the flock on the exact death/respawn frame (before the
        // frame's dead sweep) so dead runs never linger with old birds swarming spawn.
        g.OnPlayerRespawn += (playerIdx, _) =>
        {
            if (playerIdx == 0) ResetBirdCliffRun(g);
        };

        float centerX = BirdCliffMidX * Chunk.TileSize;
        float voidKillY = (BirdCliffVoidRow + 6) * Chunk.TileSize;

        g.AddTicker(_ =>
        {
            var sv = g.StageVars;

            // Safety net in case PlayerDeaths advanced without OnPlayerRespawn.
            if (g.PlayerDeaths != sv[1])
            {
                ResetBirdCliffRun(g);
                return;
            }

            sv[0]++;
            if (sv[0] > sv[2]) sv[2] = sv[0];

            // Count active (non-dying) live DiveBirds and cull any swatted far into the abyss/off-stage.
            int live = 0;
            for (int i = 0; i < g.Entities.Count; i++)
            {
                var e = g.Entities[i];
                if (e.Kind != EntityKind.DiveBird || e.IsDead) continue;
                var p = e.Body.Position;
                if (p.Y > voidKillY || MathF.Abs(p.X - centerX) > 680f || p.Y < -220f)
                {
                    e.Health = 0f;
                    continue;
                }
                if (e is DiveBirdEnemy db && db.IsDying) continue;
                live++;
            }

            // Track birds defeated since last tick.
            if (live < sv[6])
                sv[3] += sv[6] - live;

            // Escalate target flock size steadily over survival time.
            int elapsedSec = sv[0] / 60;
            int targetFlock = Math.Min(BirdCliffMaxFlock,
                BirdCliffInitialFlock + elapsedSec / BirdCliffRampSeconds);

            if (live < targetFlock && g.Frame >= sv[4])
            {
                SpawnBirdCliffBird(g, sv[5]);
                sv[5]++;
                live++;

                int ramp = Math.Min(BirdCliffBaseSpawnCd - BirdCliffMinSpawnCd, elapsedSec * 1);
                sv[4] = g.Frame + (BirdCliffBaseSpawnCd - ramp);
            }

            sv[6] = live;
            sv[7] = live;
        });
    }

    private static void RegisterBirdCliff()
    {
        Register(new Stage
        {
            Name        = "bird_cliff",
            Solo        = true,
            Terrain     = BuildBirdCliffTerrain,
            PlayerSpawn = DuelSpawn(BirdCliffMidX, BirdCliffSurface),
            VoidY       = BirdCliffVoidRow * Chunk.TileSize,
            CameraZoom  = 2.25f,
            Backdrop    = CreateFloatingIslandBackdrop(BirdCliffSurface),
            Populate    = PopulateBirdCliff,
        });
    }
}
