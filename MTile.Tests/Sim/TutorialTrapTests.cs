using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Tutorial traps (Plans/TUTORIAL_PLAN.md parcel D): the dart trap teaches guard, the
// grapeshot launcher teaches the barricade. Rules only, no tuning numbers.
//
//   dotnet test MTile.Tests/MTile.Tests.csproj --filter "FullyQualifiedName~TutorialTrapTests"
public class TutorialTrapTests(ITestOutputHelper output)
{
    private const int Cols = 80, OriginX = -40, OriginY = -8;
    private static readonly PlayerInput Idle = default;

    // A closed hall 80 tiles wide: ceiling row, 7 air rows, floor row (world y 0 is the
    // floor's top). `wallCol` (0-based column) adds a full-height wall, or -1 for none.
    private static ChunkMap Hall(int wallCol = -1)
    {
        var sb = new StringBuilder();
        sb.AppendLine(new string('X', Cols));
        for (int r = 0; r < 7; r++)
        {
            var row = new char[Cols];
            System.Array.Fill(row, '.');
            if (wallCol >= 0) row[wallCol] = 'X';
            sb.AppendLine(new string(row));
        }
        sb.AppendLine(new string('X', Cols));
        return SimTerrain.FromAscii(sb.ToString(), OriginX, OriginY);
    }

    private static readonly Vector2 PlayerSpawn = new(0f, -30f);
    private static readonly Vector2 TrapPos     = new(200f, -30f);
    private static readonly Vector2 Left        = new(-1f, 0f);

    private static PlayerInput Guarding => new() { Shift = true, MouseWorldPosition = TrapPos };

    // Run: idle for 20 frames (land), then `input` for the rest.
    private static void Run(Simulation sim, int frames, PlayerInput input, out bool hitstun, out int maxProjectiles)
    {
        hitstun = false; maxProjectiles = 0;
        for (int f = 0; f < frames; f++)
        {
            sim.Step(f < 20 ? Idle : input);
            hitstun |= sim.Player.Combat.HitstunActive;
            maxProjectiles = System.Math.Max(maxProjectiles, sim.Entities.Count(e =>
                e.Kind == EntityKind.TutorialDart || e.Kind == EntityKind.TutorialPellet));
        }
    }

    private static Simulation DartSim(float period = 20f, float phase = 1.0f)
        => new(Hall(), PlayerSpawn, g => g.SpawnEntity(TutorialDartTrap.Create(TrapPos, Left, period, phase)));

    private static Simulation ShotSim(int wallCol = -1)
        => new(Hall(wallCol), PlayerSpawn, g => g.SpawnEntity(TutorialGrapeshot.Create(TrapPos, Left)));

    [Fact]
    public void DartTrap_FiresOnItsPeriod()
    {
        var sim = new Simulation(Hall(), new Vector2(-300f, -30f),
            g => g.SpawnEntity(TutorialDartTrap.Create(TrapPos, Left, period: 0.5f, phase: 0.25f)));
        int spawned = 0, lastId = -1;
        var seen = new System.Collections.Generic.HashSet<EntityId>();
        for (int f = 0; f < 60 * 3; f++)
        {
            sim.Step(Idle);
            foreach (var e in sim.Entities)
                if (e.Kind == EntityKind.TutorialDart && seen.Add(e.Id)) spawned++;
        }
        output.WriteLine($"darts in 3 s: {spawned} (last {lastId})");
        // Shots at 0.25, 0.75, ... 2.75: six.
        Assert.InRange(spawned, 5, 7);
    }

    [Fact]
    public void Dart_UnguardedHurts_GuardedBarelyAndNoHitstun()
    {
        var open = DartSim();
        Run(open, 60 * 3, Idle, out bool openStun, out int openDarts);
        float openDmg = open.Player.Combat.DamageTaken;

        var held = DartSim();
        Run(held, 60 * 3, Guarding, out bool heldStun, out _);
        float heldDmg = held.Player.Combat.DamageTaken;
        output.WriteLine($"unguarded {openDmg:F2}, guarded {heldDmg:F2}");

        Assert.True(openDarts > 0);
        Assert.True(openDmg > 0f);
        Assert.True(heldDmg < openDmg * 0.5f, "a held guard should cost far less than no guard");
        Assert.False(heldStun, "a blocked dart must not cause hitstun");
        Assert.True(openStun, "an unguarded dart is a normal hit");
    }

    [Fact]
    public void Grapeshot_HurtsInTheOpen_EvenWhileGuarding()
    {
        var open = ShotSim();
        Run(open, 60 * 4, Idle, out _, out int pellets);
        float openDmg = open.Player.Combat.DamageTaken;

        var held = ShotSim();
        Run(held, 60 * 4, Guarding, out _, out _);
        float heldDmg = held.Player.Combat.DamageTaken;
        output.WriteLine($"open {openDmg:F2}, guarded {heldDmg:F2}, pellets {pellets}");

        Assert.True(pellets > 1, "the launcher should have fired a fan");
        Assert.True(openDmg > 0f);
        // A held guard does not block a heavy: well over a dart's chip.
        Assert.True(heldDmg > TutorialDart.BodyDamage * 0.5f);
    }

    [Fact]
    public void Grapeshot_OneVolleyIsOneHitNotOnePerPellet()
    {
        var sim = ShotSim();
        Run(sim, 60 * 4, Idle, out _, out int pellets);
        float dmg = sim.Player.Combat.DamageTaken;
        output.WriteLine($"damage {dmg:F2} from a fan of up to {pellets}");
        Assert.True(pellets > 1);
        Assert.InRange(dmg, 0.01f, TutorialPellet.BodyDamage * 1.5f);
    }

    [Fact]
    public void Grapeshot_BlockIsFullCover_AndSurvives()
    {
        // Wall at column 60 -> world x 220? No: the player is at x 0 (col 40); put the wall
        // between the player and the launcher at col 50 (world x 110).
        const int wallCol = 50;
        var sim = ShotSim(wallCol);
        Run(sim, 60 * 5, Idle, out _, out int pellets);
        output.WriteLine($"pellets {pellets}, damage {sim.Player.Combat.DamageTaken:F2}");

        Assert.True(pellets > 1, "the launcher should have fired");
        Assert.Equal(0f, sim.Player.Combat.DamageTaken);
        float wallX = (OriginX + wallCol) * Chunk.TileSize + Chunk.TileSize * 0.5f;
        for (float y = -70f; y < -5f; y += 11f)
            Assert.True(TileQuery.IsSolidAt(sim.Chunks, wallX, y), $"wall tile at y={y} was damaged");
    }

    [Fact]
    public void DartAndVolleyInFlight_RollBackToTheSameChecksum()
    {
        var sim = new Simulation(Hall(), PlayerSpawn, g =>
        {
            g.SpawnEntity(TutorialDartTrap.Create(new Vector2(200f, -30f), Left, period: 20f, phase: 1.5f));
            g.SpawnEntity(TutorialGrapeshot.Create(new Vector2(160f, -30f), Left));
        });
        // Volley fires ~1.6 s in, the dart at 1.5 s; both are in the air shortly after.
        for (int f = 0; f < 60 * 1 + 40; f++) sim.Step(Idle);
        Assert.Contains(sim.Entities, e => e.Kind == EntityKind.TutorialDart);
        Assert.Contains(sim.Entities, e => e.Kind == EntityKind.TutorialPellet);

        var snap = sim.Snapshot();
        for (int f = 0; f < 90; f++) sim.Step(Idle);
        ulong a = sim.Checksum();

        sim.Restore(snap);
        for (int f = 0; f < 90; f++) sim.Step(Idle);
        ulong b = sim.Checksum();
        Assert.Equal(a, b);
    }
}
