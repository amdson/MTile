using Microsoft.Xna.Framework;

namespace MTile;

// dummy — an open floor and one toy dummy, for feeling out what a hit does to a body.
// The dummy is a real PlayerCharacter (P2) whose controller is never driven, so it only
// ever stands - and takes every hit, carry, launch and tumble through exactly the code a
// live opponent's body would. IdleSecondary keeps Game1 from handing it to the offline bot.
//
// Unlike wall_dummy there is nothing nearby to hit it into: the end walls are 60+ tiles
// from the post, so a throw shows its whole distance. Once it has been left alone for
// ToyDummyResetSeconds it is stood back on its post at full health; it also respawns
// there if killed.
//
// Layout (160 x 48 tiles): stone floor rows 36-39 over hardened rock, hardened end walls
// (cols 0-3 and 156-159).
public static partial class Stages
{
    private const int   ToyDummyFloor = 36, ToyDummyWidth = 160;
    private const float ToyDummyResetSeconds = 2.5f;

    private static void RegisterToyDummy()
    {
        var home = DuelSpawn(ToyDummyWidth / 2 + 4, ToyDummyFloor);
        Register(new Stage {
            Name          = "dummy",
            IdleSecondary = true,
            Terrain       = () => DuelChunks(ToyDummyWidth, 48, (x, y) =>
                y >= ToyDummyFloor + 4                  ? DuelHard
              : y >= ToyDummyFloor                      ? DuelStone
              : x < 4 || x >= ToyDummyWidth - 4         ? DuelHard
              : DuelAir),
            PlayerSpawn   = DuelSpawn(ToyDummyWidth / 2 - 4, ToyDummyFloor),
            SecondSpawn   = home,
            Populate      = g =>
            {
                // SpawnSecondPlayer may already have made P2 (at SecondSpawn); otherwise
                // the stage adds it. Either way it is the dummy.
                var dummy = g.SecondaryPlayers.Count > 0
                    ? g.SecondaryPlayers[0].Player
                    : g.AddSecondaryPlayer(home).Player;
                // A spring dummy 12 tiles behind the player spawn: the same hits read on a
                // post that whips back instead of a body that flies.
                g.SpawnEntity(SpringDummy.OnTile(ToyDummyWidth / 2 - 16, ToyDummyFloor));
                int resetFrames = SimFrames.FromSeconds(ToyDummyResetSeconds, Simulation.FixedDt);
                g.AddTicker(_ =>
                {
                    if (!dummy.IsAlive) { dummy.Respawn(home); return; }
                    var c = dummy.Combat;
                    bool busy = c.HitstunActive || c.StunActive || c.Launched || c.HitstopActive
                             || (c.LastHitFrame > 0 && dummy.Frame - c.LastHitFrame < resetFrames);
                    if (busy) return;
                    dummy.Health = dummy.MaxHealth;
                    if (Vector2.DistanceSquared(dummy.Body.Position, home) > 4f * 4f)
                    {
                        dummy.Body.Position = home;
                        dummy.Body.Velocity = Vector2.Zero;
                    }
                });
            },
        });
    }
}
