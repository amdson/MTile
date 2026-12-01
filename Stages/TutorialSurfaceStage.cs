using System;
using Microsoft.Xna.Framework;

namespace MTile;

// tutorial_surface — the tutorial's final exam (Plans/TUTORIAL_PLAN.md §7): a duel under
// open sky against a bot that is strong in every respect except that it attacks less often.
//
// Opponent: Ranger (recommendation; the game's author to confirm). It is Bulldog's full
// melee kit (hit-confirmed slash strings, stab, grab, cross-up, low poke, punish, down-air,
// dash slash) plus guard, combo breaker and grab escape, plus the widest movement of the
// roster (path-planned routing: it climbs, builds up after you, drops down, corner-escapes,
// steps back, three anti-airs), plus ranged terrain use (an aimed thrown block at mid range,
// a crystal wave at 6-14 tiles, walling off an incoming wave). So the fight exercises
// movement, guard, melee strings and building at once instead of one strategy. The others
// are narrower: Bulldog/Harrier are Ranger minus routing and range; Riposte is
// footsies-only and blind to terrain; Rampart and Citadel win by a spiked fort, which on
// an open dirt plain turns the exam into "dig through a spike carpet". Vanguard is
// unfinished and was not a candidate. Ranger is also the shipped game_config default.
//
// Its ATTACK maneuvers are slowed by BotAttackCooldownScale (Net/Bot/AttackPacing.cs);
// its movement, spacing and defence run at stock timing.
//
// Layout (192 x 64 tiles): a flat dirt-over-stone plain, floor at row 44, with two low
// two-step rises (one under each flank) and two small stone-cored pillars either side of
// the middle, a shallow one-tile dip at the centre; a 4-tile dirt skin over stone (so it
// can be dug and built on), Hardened from row 52 down and as full-height end walls.
public static partial class Stages
{
    // Starting point, tune by feel: how much longer the bot waits between attacks than stock.
    private const float TutorialSurfaceAttackCooldownScale = 2.5f;
    private const string TutorialSurfaceBot = "Ranger";

    private const int TsW = 192, TsH = 64;          // multiples of 16
    private const int TsFloor = 44;                 // top solid row of the plain
    private const int TsDirtDepth = 4;              // dirt rows under any surface
    private const int TsHardRow = 52;               // Hardened from here down
    private const int TsWall = 6;                   // Hardened end-wall thickness
    private const int TsSpawnHalfGap = 16;          // spawns this many tiles either side of centre

    private static void RegisterTutorialSurface()
    {
        int mid = TsW / 2;
        var p1 = DuelSpawn(mid - TsSpawnHalfGap, TsSurface(mid - TsSpawnHalfGap));
        var p2 = DuelSpawn(mid + TsSpawnHalfGap, TsSurface(mid + TsSpawnHalfGap));
        Register(new Stage {
            Name        = "tutorial_surface",
            Versus      = true,
            BotOpponent = TutorialSurfaceBot,
            BotAttackCooldownScale = TutorialSurfaceAttackCooldownScale,
            Terrain     = () => TutorialSurfaceChunks(),
            PlayerSpawn = p1,
            SecondSpawn = p2,
            Populate    = g =>
            {
                // The duel exists whatever GameConfig.SpawnSecondPlayer says: reuse P2 if the
                // config made it (at SecondSpawn), otherwise add it here.
                if (g.SecondaryPlayers.Count > 0) return;
                var opp = g.AddSecondaryPlayer(p2).Player;
                // A stage-added P2 has no sim-side second spawn (Simulation only records one
                // when the config spawns P2), so the sim's death respawn puts it at the world
                // origin. Stateless fix-up, safe under rollback: the frame after, move it home.
                g.AddTicker(_ => { if (opp.Body.Position == Vector2.Zero) opp.Respawn(p2); });
            },
        });
    }

    // Top solid row at column x (smaller = higher).
    private static int TsSurface(int x)
    {
        int mid = TsW / 2;
        // Pillars: 2 wide, 5 tall, either side of the spawns' middle ground.
        if (x == mid - 26 || x == mid - 25 || x == mid + 25 || x == mid + 26) return TsFloor - 5;
        // Low rises: a one-tile step up, then a second one, under each flank.
        int left = mid - 56, right = mid + 40;    // each rise spans [start, start + 16)
        foreach (int s in new[] { left, right })
        {
            if (x >= s + 4 && x < s + 12) return TsFloor - 2;
            if (x >= s && x < s + 16)     return TsFloor - 1;
        }
        // A shallow dip at the centre.
        if (x >= mid - 3 && x < mid + 3) return TsFloor + 1;
        return TsFloor;
    }

    private static ChunkMap TutorialSurfaceChunks()
    {
        var chunks = new ChunkMap();
        for (int cx = 0; cx < TsW / 16; cx++)
            for (int cy = 0; cy < TsH / 16; cy++)
            {
                var ch = new Chunk { ChunkPos = new Point(cx, cy) };
                for (int lx = 0; lx < 16; lx++)
                    for (int ly = 0; ly < 16; ly++)
                    {
                        int x = cx * 16 + lx, y = cy * 16 + ly;
                        TileType type;
                        if (x < TsWall || x >= TsW - TsWall || y >= TsHardRow) type = TileType.Hardened;
                        else
                        {
                            int surf = TsSurface(x);
                            if (y < surf) continue;   // open sky
                            type = y - surf < TsDirtDepth ? TileType.Dirt : TileType.Stone;
                        }
                        ch.Tiles[lx, ly].IsSolid = true;
                        ch.Tiles[lx, ly].Type    = type;
                    }
                chunks[ch.ChunkPos] = ch;
            }
        return chunks;
    }
}
