using System;
using Microsoft.Xna.Framework;

namespace MTile;

// hand — the Hand boss arena (Entities/Enemies/Types/HandBossEnemy.cs). Built in code.
//
// Layout (64 x 48 tiles): a closed Hardened box with an open interior of 44 x 28 tiles
// (cols 10..53, rows 12..39; floor surface at row 40, a real ceiling at row 11). The boss
// reads its arena by scanning out to the Hardened walls, so the whole shell is Hardened:
// its blasts can crater only built terrain, and the arena can never be dug out. Two low
// Hardened ledges near the walls (4 wide, 6 rows above the floor) help reach the hand.
// The hand hangs at the centre column, 11 rows above the floor. You start on the left.
// The boss respawns 4 s after it dies (same beat as the other boss stages).
public static partial class Stages
{
    public const int HandArenaLeft = 10, HandArenaRight = 53, HandArenaTop = 12, HandArenaFloor = 40;
    public static readonly Vector2 HandBossSpawn = new(32 * Chunk.TileSize, 29 * Chunk.TileSize);

    private static void RegisterHandBoss()
    {
        Register(new Stage {
            Name        = "hand",
            Terrain     = () => DuelChunks(64, 48, HandArenaCell),
            PlayerSpawn = DuelSpawn(16, HandArenaFloor),
            SecondSpawn = DuelSpawn(48, HandArenaFloor),
            AmbientLight = Stage.SealedHallLight,   // a closed box: no sky reaches it
            CameraZoom  = 2.0f,   // the whole 44 x 28 interior on a 1000 px window
            Populate    = PopulateHandBoss,
        });
    }

    private static char HandArenaCell(int x, int y)
    {
        bool interior = x >= HandArenaLeft && x <= HandArenaRight && y >= HandArenaTop && y < HandArenaFloor;
        if (!interior) return DuelHard;
        bool ledgeRow = y == HandArenaFloor - 6;
        if (ledgeRow && (x <= HandArenaLeft + 3 || x >= HandArenaRight - 3)) return DuelHard;
        return DuelAir;
    }

    private static void PopulateHandBoss(Simulation g)
    {
        g.SpawnEntity(new HandBossEnemy(HandBossSpawn));
        int period = SimFrames.FromSeconds(4f, Simulation.FixedDt);
        g.AddTicker(t =>
        {
            int frame = (int)MathF.Round(t / Simulation.FixedDt);
            if (frame == 0 || frame % period != 0) return;
            foreach (var e in g.Entities)
                if (e.Kind == EntityKind.HandBoss && !e.IsDead) return;
            g.SpawnEntity(new HandBossEnemy(HandBossSpawn));
        });
    }
}
