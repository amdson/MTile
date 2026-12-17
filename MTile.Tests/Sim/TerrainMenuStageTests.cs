using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// The website's menu background: Garden ground, one tree, the player standing beside it.
public class TerrainMenuStageTests
{
    private readonly ITestOutputHelper _out;
    public TerrainMenuStageTests(ITestOutputHelper o) => _out = o;

    private static string LevelsDir()
    {
        for (string d = System.AppContext.BaseDirectory; d != null; d = System.IO.Path.GetDirectoryName(d))
            if (System.IO.File.Exists(System.IO.Path.Combine(d, "Levels", "menu.json"))) return System.IO.Path.Combine(d, "Levels");
        throw new System.IO.DirectoryNotFoundException("Levels/menu.json");
    }

    [Fact]
    public void MenuStage_HasOneTree_AndThePlayerStandsBesideIt()
    {
        var stage = Stages.Get(Stages.MenuStageName);
        Assert.NotNull(stage.Scene);
        Assert.Null(LobbyStages.Find(stage.Name));   // a picture, not a level anyone can pick
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = false }, new Stage {
            Name = stage.Name, TerrainConfig = System.IO.Path.Combine(LevelsDir(), stage.TerrainConfig),
            PlayerSpawn = stage.PlayerSpawn, Populate = stage.Populate });
        for (int i = 0; i < 120; i++) sim.Step(default);

        int px = (int)System.MathF.Floor(sim.Player.Body.Position.X / Chunk.TileSize);
        int py = (int)System.MathF.Floor(sim.Player.Body.Position.Y / Chunk.TileSize);
        var sb = new StringBuilder();
        int wood = 0, leaves = 0;
        for (int y = py - 24; y <= py + 6; y++)
        {
            for (int x = Stages.MenuTreeX - 32; x <= Stages.MenuTreeX + 24; x++)
            {
                bool solid = sim.Chunks.GetCellState(x, y) == TileState.Solid;
                var t = sim.Chunks.GetCellType(x, y);
                if (solid && t == TileType.Wood) wood++;
                if (solid && t == TileType.Leaves) leaves++;
                sb.Append(x == px && y == py ? 'P' : !solid ? '.' : t == TileType.Wood ? 'W' : t == TileType.Leaves ? 'l' : '#');
            }
            sb.AppendLine();
        }
        _out.WriteLine(sb.ToString());
        Assert.True(wood > 20 && leaves > 60, $"wood {wood}, leaves {leaves}");
        Assert.True(sim.Player.IsGrounded);
        Assert.InRange(px, Stages.MenuTreeX + 3, Stages.MenuTreeX + 9);
    }
}
