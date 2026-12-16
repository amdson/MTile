using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Hopshot (Entities/Enemies/Types/HopshotEnemy.cs): hop to a firing spot, then barrage.
// These pin the RULES of the loop (hop before firing, back off when crowded,
// rollback-safe), not its tuning numbers.
public class HopshotEnemyTests(ITestOutputHelper output)
{
    private const int Width = 90, OriginTileX = -10, FloorTileY = 8;
    private const float FloorTopY = FloorTileY * Chunk.TileSize;

    // Open air over a flat floor two tiles thick.
    private static ChunkMap Floor()
    {
        var sb = new StringBuilder();
        for (int y = 0; y < FloorTileY; y++) sb.Append(new string('O', Width)).Append('\n');
        sb.Append(new string('X', Width)).Append('\n').Append(new string('X', Width));
        return SimTerrain.FromAscii(sb.ToString(), originTileX: OriginTileX, originTileY: 0);
    }

    private static Simulation Build(float playerX, float botX) =>
        new(Floor(), new Vector2(playerX, FloorTopY - 12f),
            g => g.SpawnEntity(EntityFactory.CreateEnemy(EntityKind.Hopshot, new Vector2(botX, FloorTopY - 10f))));

    private static readonly PlayerInput Idle = default;

    [Fact]
    public void Hopshot_HopsBeforeItFires_ThenHitsAStandingTarget()
    {
        var sim = Build(playerX: 150f, botX: 400f);
        var bot = First(sim, EntityKind.Hopshot);
        float restY = float.NaN;

        int firstAir = -1, firstShot = -1, shots = 0;
        var seen = new HashSet<EntityId>();
        for (int f = 0; f < 600; f++)
        {
            sim.Step(Idle);
            if (f == 20) restY = bot.Body.Position.Y;                       // settled on the floor
            if (f > 20 && firstAir < 0 && bot.Body.Position.Y < restY - 6f) firstAir = f;
            foreach (var e in sim.Entities)
                if (e.Kind == EntityKind.HopshotBolt && seen.Add(e.Id))
                {
                    shots++;
                    if (firstShot < 0) firstShot = f;
                }
        }

        output.WriteLine($"first airborne f{firstAir}, first shot f{firstShot}, {shots} shots, " +
                         $"player took {sim.Player.Combat.DamageTaken:F2}, bot at x={bot.Body.Position.X:F0}");
        Assert.True(firstAir >= 0, "Hopshot never left the ground.");
        Assert.True(firstShot >= 0, "Hopshot never fired.");
        Assert.True(firstAir < firstShot, "Hopshot fired before relocating.");
        Assert.True(shots >= HopshotTuning.Shots, "Hopshot did not get a full burst out.");
        Assert.True(sim.Player.Combat.DamageTaken > 0f, "The barrage never hit a target standing still.");
    }

    [Fact]
    public void Hopshot_CrowdedByTheTarget_HopsAwayInsteadOfFiring()
    {
        // Start inside its minimum firing range.
        var sim = Build(playerX: 300f, botX: 330f);
        var bot = First(sim, EntityKind.Hopshot);

        for (int f = 0; f < 240; f++) sim.Step(Idle);

        float dist = Vector2.Distance(bot.Body.Position, sim.Player.Body.Position);
        output.WriteLine($"distance after 4 s: {dist:F0}px");
        Assert.True(dist > HopshotTuning.ShootMinRange, $"Hopshot stayed crowded ({dist:F0}px).");
    }

    [Fact]
    public void Hopshot_SurvivesASnapshotRoundTrip()
    {
        const int N = 420;
        PlayerInput At(int f) => new() { Right = f % 50 < 20, Left = f % 50 >= 35, Space = f % 45 < 3 };

        // Snapshot at several points so the capture lands in a rest, a crouch, a
        // flight and a barrage.
        foreach (int k in new[] { 45, 80, 100, 130, 160, 200 })
        {
            var live = Build(playerX: 150f, botX: 400f);
            for (int f = 0; f < k; f++) live.Step(At(f));
            var snap = live.Snapshot();

            var liveTrace = new List<string>();
            for (int f = k; f < N; f++) { live.Step(At(f)); liveTrace.Add(Probe(live)); }

            live.Restore(snap);
            for (int f = k; f < N; f++)
            {
                live.Step(At(f));
                Assert.True(liveTrace[f - k] == Probe(live), $"Snapshot at f{k}: diverged at replay frame {f}.");
            }
        }
    }

    [Fact]
    public void Bolt_BurstsOnABlock_AndEnoughOfThemBreakIt()
    {
        var sim = Build(playerX: 150f, botX: 700f);
        int gtx = 30, gty = FloorTileY;                       // a floor cell well away from both
        Assert.True(sim.Chunks.IsSolidCell(gtx, gty));
        var above = new Vector2((gtx + 0.5f) * Chunk.TileSize, FloorTopY - 40f);

        int fired = 0;
        for (int f = 0; f < 400 && sim.Chunks.IsSolidCell(gtx, gty); f++)
        {
            if (f % 10 == 0)
            {
                sim.SpawnEntity(new HopshotBolt(above, new Vector2(0f, 600f), sim.HitIds.Next(), Faction.Enemy));
                fired++;
            }
            sim.Step(Idle);
        }
        output.WriteLine($"{fired} bolts to break the cell");
        Assert.False(sim.Chunks.IsSolidCell(gtx, gty), "Bolts never broke the block they burst on.");

        // Spent bolts clean themselves up.
        for (int f = 0; f < 120; f++) sim.Step(Idle);
        foreach (var e in sim.Entities) Assert.NotEqual(EntityKind.HopshotBolt, e.Kind);
    }

    private static Entity First(Simulation sim, EntityKind kind)
    {
        foreach (var e in sim.Entities) if (e.Kind == kind) return e;
        Assert.Fail($"No {kind} in the simulation.");
        return null;
    }

    private static string Probe(Simulation sim)
    {
        var sb = new StringBuilder();
        var p  = sim.Player;
        sb.Append($"P|{Bits(p.Body.Position.X)},{Bits(p.Body.Position.Y)}|hp{Bits(p.Combat.DamageTaken)}\n");
        foreach (var e in sim.Entities)
            sb.Append($"E{e.Id}:{e.Kind}|{Bits(e.Body.Position.X)},{Bits(e.Body.Position.Y)};")
              .Append($"{Bits(e.Body.Velocity.X)},{Bits(e.Body.Velocity.Y)}|hp{Bits(e.Health)}\n");
        return sb.ToString();
    }

    private static int Bits(float f) => System.BitConverter.SingleToInt32Bits(f);
}
